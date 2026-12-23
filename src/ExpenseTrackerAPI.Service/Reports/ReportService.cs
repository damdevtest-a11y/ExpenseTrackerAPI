using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Categories;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Reports;

public interface IReportService
{
    Task<ServiceResult<SummaryResponse>> SummaryAsync(DateOnly? from, DateOnly? to);
    Task<ServiceResult<YearBalanceResponse>> BalanceAsync(int? year);
    Task<ServiceResult<DailyTotalsResponse>> DailyTotalsAsync(DateOnly? from, DateOnly? to);
    Task<ServiceResult<MonthBudgetStatusResponse>> MonthBudgetStatusAsync(string? month);
    Task<ServiceResult<DayBudgetStatusResponse>> DayBudgetStatusAsync(DateOnly? date);
}

public sealed class ReportService : IReportService
{
    private readonly ExpenseDbContext _db;
    private readonly IWorkspaceClock _clock;

    public ReportService(ExpenseDbContext db, IWorkspaceClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<SummaryResponse>> SummaryAsync(DateOnly? from, DateOnly? to)
    {
        var today = await _clock.TodayAsync();
        if (DateRange.Resolve(from, to, today, out var range) is { } error)
            return ServiceResult<SummaryResponse>.Invalid(error);

        var byCategory = await In(range)
            .GroupBy(e => e.CategoryId)
            .Select(g => new { CategoryId = g.Key, Total = g.Sum(e => e.Amount), Count = g.Count() })
            .ToListAsync();
        var byMethod = await In(range)
            .GroupBy(e => e.PaymentMethod)
            .Select(g => new { PaymentMethod = g.Key, Total = g.Sum(e => e.Amount), Count = g.Count() })
            .ToListAsync();
        // The same number of days, ending the day before.
        var previous = new DateRange(range.From.AddDays(-range.Days), range.From.AddDays(-1));
        var before = await In(previous)
            .GroupBy(e => e.CategoryId)
            .Select(g => new { CategoryId = g.Key, Total = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(g => g.CategoryId, g => g.Total);
        var income = await _db.Income.Where(i => i.Date >= range.From && i.Date <= range.To).SumAsync(i => i.Amount);
        var categories = await CategoriesAsync();

        var total = byCategory.Sum(c => c.Total);
        var previousTotal = before.Values.Sum();
        // Days before the first expense ever are not no-spend days: nothing was being logged yet.
        var firstLogged = await _db.Expenses.MinAsync(e => (DateOnly?)e.Date);
        var counted = firstLogged > range.From && firstLogged <= range.To ? new DateRange(firstLogged.Value, range.To) : range;

        return ServiceResult<SummaryResponse>.Ok(new SummaryResponse
        {
            From = range.From,
            To = range.To,
            Total = total,
            Count = byCategory.Sum(c => c.Count),
            DailyAverage = decimal.Round(total / DaysSoFar(counted, today), 2),
            PreviousFrom = previous.From,
            PreviousTo = previous.To,
            PreviousTotal = previousTotal,
            ChangePercent = Change(previousTotal, total),
            IncomeTotal = income,
            Net = income - total,
            HasIncome = await _db.Income.AnyAsync(),
            ByCategory = byCategory
                .Select(c => new CategoryShare
                {
                    Category = categories[c.CategoryId],
                    Total = c.Total,
                    Count = c.Count,
                    Percent = Percent(c.Total, total),
                    Previous = before.GetValueOrDefault(c.CategoryId),
                    ChangePercent = Change(before.GetValueOrDefault(c.CategoryId), c.Total),
                    IsNew = !before.ContainsKey(c.CategoryId)
                })
                .OrderByDescending(c => c.Total).ThenBy(c => c.Category.Name)
                .ToList(),
            ByPaymentMethod = byMethod
                .Select(m => new PaymentMethodShare
                {
                    PaymentMethod = m.PaymentMethod,
                    Total = m.Total,
                    Count = m.Count,
                    Percent = Percent(m.Total, total)
                })
                .OrderByDescending(m => m.Total).ThenBy(m => m.PaymentMethod)
                .ToList()
        });
    }

    public async Task<ServiceResult<YearBalanceResponse>> BalanceAsync(int? year)
    {
        var shown = year ?? (await _clock.TodayAsync()).Year;
        if (shown is < 2000 or > 2100)
            return ServiceResult<YearBalanceResponse>.Invalid("Year must be between 2000 and 2100.");

        var range = new DateRange(new DateOnly(shown, 1, 1), new DateOnly(shown, 12, 31));
        var spent = await In(range)
            .GroupBy(e => e.Date.Month)
            .Select(g => new { Month = g.Key, Total = g.Sum(e => e.Amount) })
            .ToDictionaryAsync(g => g.Month, g => g.Total);
        var income = await _db.Income.Where(i => i.Date >= range.From && i.Date <= range.To)
            .GroupBy(i => i.Date.Month)
            .Select(g => new { Month = g.Key, Total = g.Sum(i => i.Amount) })
            .ToDictionaryAsync(g => g.Month, g => g.Total);

        return ServiceResult<YearBalanceResponse>.Ok(new YearBalanceResponse
        {
            Year = shown,
            Income = income.Values.Sum(),
            Spent = spent.Values.Sum(),
            Net = income.Values.Sum() - spent.Values.Sum(),
            HasIncome = await _db.Income.AnyAsync(),
            Months = Enumerable.Range(1, 12)
                .Select(month => new MonthBalance
                {
                    Month = Months.Of(new DateOnly(shown, month, 1)),
                    Income = income.GetValueOrDefault(month),
                    Spent = spent.GetValueOrDefault(month),
                    Net = income.GetValueOrDefault(month) - spent.GetValueOrDefault(month)
                })
                .ToList()
        });
    }

    public async Task<ServiceResult<DailyTotalsResponse>> DailyTotalsAsync(DateOnly? from, DateOnly? to)
    {
        if (DateRange.Resolve(from, to, await _clock.TodayAsync(), out var range) is { } error)
            return ServiceResult<DailyTotalsResponse>.Invalid(error);

        var spent = await In(range)
            .GroupBy(e => e.Date)
            .Select(g => new DayTotal { Date = g.Key, Total = g.Sum(e => e.Amount), Count = g.Count() })
            .ToDictionaryAsync(d => d.Date);

        return ServiceResult<DailyTotalsResponse>.Ok(new DailyTotalsResponse
        {
            From = range.From,
            To = range.To,
            Total = spent.Values.Sum(d => d.Total),
            Days = Enumerable.Range(0, range.Days)
                .Select(i => range.From.AddDays(i))
                .Select(date => spent.GetValueOrDefault(date) ?? new DayTotal { Date = date })
                .ToList()
        });
    }

    public async Task<ServiceResult<MonthBudgetStatusResponse>> MonthBudgetStatusAsync(string? month)
    {
        month ??= Months.Of(await _clock.TodayAsync());
        if (!Months.TryParse(month, out var firstDay))
            return ServiceResult<MonthBudgetStatusResponse>.Invalid(Months.InvalidMessage);

        var budgets = await BudgetsAsync(month);
        var spent = await SpentAsync(new DateRange(firstDay, firstDay.AddMonths(1).AddDays(-1)));

        return ServiceResult<MonthBudgetStatusResponse>.Ok(new MonthBudgetStatusResponse
        {
            Month = month,
            Overall = Overall(budgets, BudgetPeriod.Monthly, spent),
            Categories = PerCategory(budgets, BudgetPeriod.Monthly, spent),
            DailyLimits = budgets
                .Where(b => b.Period == BudgetPeriod.Daily)
                .Select(b => new DailyLimitSummary
                {
                    BudgetId = b.Id,
                    Category = b.Category == null ? null : CategoryMapping.ToSummary(b.Category),
                    Limit = b.Amount,
                    DaysOver = spent
                        .Where(s => b.CategoryId == null || s.CategoryId == b.CategoryId)
                        .GroupBy(s => s.Date)
                        .Count(day => day.Sum(s => s.Total) > b.Amount)
                })
                .ToList()
        });
    }

    public async Task<ServiceResult<DayBudgetStatusResponse>> DayBudgetStatusAsync(DateOnly? date)
    {
        var day = date ?? await _clock.TodayAsync();
        var budgets = await BudgetsAsync(Months.Of(day));
        var spent = await SpentAsync(new DateRange(day, day));

        return ServiceResult<DayBudgetStatusResponse>.Ok(new DayBudgetStatusResponse
        {
            Date = day,
            Overall = Overall(budgets, BudgetPeriod.Daily, spent),
            Categories = PerCategory(budgets, BudgetPeriod.Daily, spent)
        });
    }

    private sealed record Spent(DateOnly Date, Guid CategoryId, decimal Total);

    private IQueryable<Expense> In(DateRange range) =>
        _db.Expenses.AsNoTracking().Where(e => e.Date >= range.From && e.Date <= range.To);

    // Totals per day and category, enough to work out any budget of a month.
    private Task<List<Spent>> SpentAsync(DateRange range) =>
        In(range)
            .GroupBy(e => new { e.Date, e.CategoryId })
            .Select(g => new Spent(g.Key.Date, g.Key.CategoryId, g.Sum(e => e.Amount)))
            .ToListAsync();

    // Overall first, then by category name.
    private async Task<List<Budget>> BudgetsAsync(string month)
    {
        var budgets = await _db.Budgets.AsNoTracking().Include(b => b.Category).Where(b => b.Month == month).ToListAsync();
        return budgets.OrderBy(b => b.CategoryId != null).ThenBy(b => b.Category?.Name).ToList();
    }

    // Archived ones too: past spending still belongs to them.
    private async Task<Dictionary<Guid, CategorySummary>> CategoriesAsync() =>
        (await _db.Categories.AsNoTracking().ToListAsync()).ToDictionary(c => c.Id, CategoryMapping.ToSummary);

    private static BudgetProgress Overall(List<Budget> budgets, BudgetPeriod period, List<Spent> spent) =>
        Progress(budgets.FirstOrDefault(b => b.Period == period && b.CategoryId == null), spent.Sum(s => s.Total));

    private static List<BudgetProgress> PerCategory(List<Budget> budgets, BudgetPeriod period, List<Spent> spent) =>
        budgets
            .Where(b => b.Period == period && b.CategoryId != null)
            .Select(b => Progress(b, spent.Where(s => s.CategoryId == b.CategoryId).Sum(s => s.Total)))
            .ToList();

    private static BudgetProgress Progress(Budget? budget, decimal spent)
    {
        if (budget == null)
            return new BudgetProgress { Spent = spent };

        return new BudgetProgress
        {
            BudgetId = budget.Id,
            Category = budget.Category == null ? null : CategoryMapping.ToSummary(budget.Category),
            Budget = budget.Amount,
            Spent = spent,
            Remaining = budget.Amount - spent,
            PercentUsed = Percent(spent, budget.Amount),
            // Compared exactly, not by the rounded percentage.
            Status = spent > budget.Amount ? BudgetStatus.Over
                : spent >= budget.Amount * 0.8m ? BudgetStatus.Warning
                : BudgetStatus.Ok
        };
    }

    private static decimal Percent(decimal part, decimal whole) =>
        whole == 0 ? 0 : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);

    // Null when there was nothing before, since no percentage describes that.
    private static decimal? Change(decimal before, decimal now) =>
        before == 0 ? null : decimal.Round((now - before) / before * 100, 1, MidpointRounding.AwayFromZero);

    private static int DaysSoFar(DateRange range, DateOnly today)
    {
        var end = range.To < today ? range.To : today;
        return Math.Max(1, end.DayNumber - range.From.DayNumber + 1);
    }
}
