using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;
using IncomeEntry = ExpenseTrackerAPI.Domain.Models.Income;

namespace ExpenseTrackerAPI.Service.Incomes;

public interface IIncomeService
{
    Task<ServiceResult<PagedResult<IncomeResponse>>> ListAsync(DateOnly? from, DateOnly? to, int page, int pageSize);
    Task<ServiceResult<IncomeResponse>> GetAsync(Guid id);
    Task<ServiceResult<IncomeResponse>> CreateAsync(IncomeRequest request);
    Task<ServiceResult<IncomeResponse>> UpdateAsync(Guid id, IncomeRequest request);
    Task<ServiceResult<bool>> DeleteAsync(Guid id);
}

public sealed class IncomeService : IIncomeService
{
    private const string NotFoundMessage = "Income not found.";

    private readonly ExpenseDbContext _db;
    private readonly IWorkspaceClock _clock;

    public IncomeService(ExpenseDbContext db, IWorkspaceClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<PagedResult<IncomeResponse>>> ListAsync(DateOnly? from, DateOnly? to, int page, int pageSize)
    {
        if (DateRange.Resolve(from, to, await _clock.TodayAsync(), out var range) is { } error)
            return ServiceResult<PagedResult<IncomeResponse>>.Invalid(error);

        var income = _db.Income.AsNoTracking()
            .Where(i => i.Date >= range.From && i.Date <= range.To)
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.CreatedAt).ThenBy(i => i.Id);

        return ServiceResult<PagedResult<IncomeResponse>>.Ok(await Paging.PageAsync(income, page, pageSize, ToResponse));
    }

    public async Task<ServiceResult<IncomeResponse>> GetAsync(Guid id)
    {
        var income = await _db.Income.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        return income == null
            ? ServiceResult<IncomeResponse>.NotFound(NotFoundMessage)
            : ServiceResult<IncomeResponse>.Ok(ToResponse(income));
    }

    public async Task<ServiceResult<IncomeResponse>> CreateAsync(IncomeRequest request)
    {
        var today = await _clock.TodayAsync();
        var income = new IncomeEntry { Date = request.Date ?? today };
        if ((EntryDates.Validate(income.Date, today) ?? Apply(income, request)) is { } error)
            return ServiceResult<IncomeResponse>.Invalid(error);

        _db.Income.Add(income);
        await _db.SaveChangesAsync();
        return ServiceResult<IncomeResponse>.Ok(ToResponse(income), "Income added.");
    }

    public async Task<ServiceResult<IncomeResponse>> UpdateAsync(Guid id, IncomeRequest request)
    {
        var income = await _db.Income.FirstOrDefaultAsync(i => i.Id == id);
        if (income == null)
            return ServiceResult<IncomeResponse>.NotFound(NotFoundMessage);

        string? error = null;
        if (request.Date is { } date && date != income.Date)
        {
            error = EntryDates.Validate(date, await _clock.TodayAsync());
            income.Date = date;
        }

        error ??= Apply(income, request);
        if (error != null)
            return ServiceResult<IncomeResponse>.Invalid(error);

        await _db.SaveChangesAsync();
        return ServiceResult<IncomeResponse>.Ok(ToResponse(income), "Income saved.");
    }

    public async Task<ServiceResult<bool>> DeleteAsync(Guid id)
    {
        var income = await _db.Income.FirstOrDefaultAsync(i => i.Id == id);
        if (income == null)
            return ServiceResult<bool>.NotFound(NotFoundMessage);

        _db.Income.Remove(income);
        await _db.SaveChangesAsync();
        return ServiceResult<bool>.Ok(true, "Income deleted.");
    }

    private static string? Apply(IncomeEntry income, IncomeRequest request)
    {
        if (Money.Validate(request.Amount) is { } amountError)
            return amountError;

        var source = Validation.Clean(request.Source);
        if (source == null || source.Length > 100)
            return "Enter where the income came from (up to 100 characters).";

        var notes = Validation.Clean(request.Notes);
        if (notes?.Length > 1000)
            return "Notes can be up to 1000 characters.";

        income.Amount = request.Amount!.Value;
        income.Source = source;
        income.Notes = notes;
        return null;
    }

    private static IncomeResponse ToResponse(IncomeEntry income) => new()
    {
        Id = income.Id,
        Amount = income.Amount,
        Date = income.Date,
        Source = income.Source,
        Notes = income.Notes,
        CreatedAt = income.CreatedAt,
        UpdatedAt = income.UpdatedAt
    };
}
