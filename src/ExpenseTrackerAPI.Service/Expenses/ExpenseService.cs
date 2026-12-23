using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Categories;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Expenses;

public interface IExpenseService
{
    Task<ServiceResult<PagedResult<ExpenseResponse>>> ListAsync(ExpenseFilter filter, string? sort, int page, int pageSize);
    Task<ServiceResult<ExpenseResponse>> GetAsync(Guid id);
    Task<ServiceResult<DailyExpensesResponse>> GetDayAsync(DateOnly? date);
    Task<ServiceResult<List<FrequentExpenseResponse>>> FrequentAsync(int take);
    Task<ServiceResult<ExpenseResponse>> CreateAsync(ExpenseRequest request);
    Task<ServiceResult<BatchExpensesResponse>> CreateBatchAsync(BatchExpensesRequest request);
    Task<ServiceResult<ExpenseResponse>> UpdateAsync(Guid id, ExpenseRequest request);
    Task<ServiceResult<bool>> DeleteAsync(Guid id);
}

public sealed class ExpenseService : IExpenseService
{
    public const string NotFoundMessage = "Expense not found.";
    // The same for an ID that doesn't exist and one from another workspace.
    public const string UnknownCategory = "Choose one of your categories.";
    public const string ArchivedCategory = "This category is archived. Unarchive it or choose another.";
    public const string NoActiveCategories = "Add or unarchive a category first.";
    public const string EmptyRequestId = "ClientRequestId can't be all zeros.";

    private readonly ExpenseDbContext _db;
    private readonly IWorkspaceClock _clock;

    public ExpenseService(ExpenseDbContext db, IWorkspaceClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<PagedResult<ExpenseResponse>>> ListAsync(ExpenseFilter filter, string? sort, int page, int pageSize)
    {
        var error = DateRange.Resolve(filter.From, filter.To, await _clock.TodayAsync(), out var range);
        if (error != null)
            return ServiceResult<PagedResult<ExpenseResponse>>.Invalid(error);

        var sorted = ExpenseQueries.Sort(_db.Expenses.AsNoTracking().Matching(filter, range), sort);
        if (sorted == null)
            return ServiceResult<PagedResult<ExpenseResponse>>.Invalid(ExpenseQueries.InvalidSort);

        var expenses = await Paging.PageAsync(sorted.Include(e => e.Category), page, pageSize, e => e);
        var withReceipt = await WithReceiptAsync(expenses.Items);

        return ServiceResult<PagedResult<ExpenseResponse>>.Ok(new PagedResult<ExpenseResponse>
        {
            Items = expenses.Items.Select(e => ExpenseMapping.ToResponse(e, withReceipt.Contains(e.Id))).ToList(),
            Page = expenses.Page,
            PageSize = expenses.PageSize,
            TotalCount = expenses.TotalCount,
            TotalPages = expenses.TotalPages
        });
    }

    public async Task<ServiceResult<ExpenseResponse>> GetAsync(Guid id)
    {
        var expense = await _db.Expenses.AsNoTracking().Include(e => e.Category).FirstOrDefaultAsync(e => e.Id == id);
        return expense == null
            ? ServiceResult<ExpenseResponse>.NotFound(NotFoundMessage)
            : ServiceResult<ExpenseResponse>.Ok(ExpenseMapping.ToResponse(expense, await HasReceiptAsync(id)));
    }

    public async Task<ServiceResult<DailyExpensesResponse>> GetDayAsync(DateOnly? date)
    {
        var day = date ?? await _clock.TodayAsync();
        var expenses = await _db.Expenses.AsNoTracking()
            .Include(e => e.Category)
            .Where(e => e.Date == day)
            .OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .ToListAsync();
        var withReceipt = await WithReceiptAsync(expenses);

        return ServiceResult<DailyExpensesResponse>.Ok(new DailyExpensesResponse
        {
            Date = day,
            Total = expenses.Sum(e => e.Amount),
            Count = expenses.Count,
            Items = expenses.Select(e => ExpenseMapping.ToResponse(e, withReceipt.Contains(e.Id))).ToList(),
            ByCategory = expenses
                .GroupBy(e => e.CategoryId)
                .Select(g => new CategoryTotal
                {
                    Category = CategoryMapping.ToSummary(g.First().Category!),
                    Total = g.Sum(e => e.Amount),
                    Count = g.Count()
                })
                .OrderByDescending(t => t.Total).ThenBy(t => t.Category.Name)
                .ToList()
        });
    }

    // What was bought most often in the last 90 days, counted from the expenses themselves.
    public async Task<ServiceResult<List<FrequentExpenseResponse>>> FrequentAsync(int take)
    {
        take = Math.Clamp(take, 1, 50);
        var since = (await _clock.TodayAsync()).AddDays(-90);

        var frequent = await _db.Expenses.AsNoTracking()
            .Where(e => e.Date > since && !e.Category!.IsArchived)
            .GroupBy(e => new { e.Description, e.CategoryId, e.Amount })
            .Select(g => new
            {
                g.Key.Description,
                g.Key.CategoryId,
                g.Key.Amount,
                Count = g.Count(),
                LastDate = g.Max(e => e.Date),
                LastAdded = g.Max(e => e.CreatedAt)
            })
            .OrderByDescending(f => f.Count).ThenByDescending(f => f.LastDate).ThenByDescending(f => f.LastAdded)
            .Take(take)
            .ToListAsync();
        var categories = await CategoriesAsync();

        return ServiceResult<List<FrequentExpenseResponse>>.Ok(frequent
            .Select(f => new FrequentExpenseResponse
            {
                Description = f.Description,
                Category = CategoryMapping.ToSummary(categories[f.CategoryId]),
                Amount = f.Amount,
                Count = f.Count,
                LastDate = f.LastDate
            })
            .ToList());
    }

    public Task<ServiceResult<ExpenseResponse>> CreateAsync(ExpenseRequest request) =>
        OnceMoreIfRacedAsync(() => AddAsync(request));

    private async Task<ServiceResult<ExpenseResponse>> AddAsync(ExpenseRequest request)
    {
        if (request.ClientRequestId == Guid.Empty)
            return ServiceResult<ExpenseResponse>.Invalid(EmptyRequestId);

        // Before validating: a repeat succeeds even if, say, its category was archived meanwhile.
        if ((await AlreadySavedAsync([request.ClientRequestId])).Values.SingleOrDefault() is { } saved)
            return ServiceResult<ExpenseResponse>.Ok(ExpenseMapping.ToResponse(saved, await HasReceiptAsync(saved.Id)), "Expense added.");

        var today = await _clock.TodayAsync();
        var expense = new Expense
        {
            Date = request.Date ?? today,
            PaymentMethod = PaymentMethod.Cash,
            ClientRequestId = request.ClientRequestId
        };

        var error = EntryDates.Validate(expense.Date, today)
            ?? Apply(expense, request.Amount, request.PaymentMethod, request.Description, request.Notes)
            ?? SetCategory(expense, request.CategoryId, await CategoriesAsync());
        if (error != null)
            return ServiceResult<ExpenseResponse>.Invalid(error);

        _db.Expenses.Add(expense);
        return await SaveAsync()
            ? ServiceResult<ExpenseResponse>.Ok(ExpenseMapping.ToResponse(expense, hasReceipt: false), "Expense added.")
            : ServiceResult<ExpenseResponse>.Invalid(UnknownCategory);
    }

    public Task<ServiceResult<BatchExpensesResponse>> CreateBatchAsync(BatchExpensesRequest request)
    {
        if (request.Items?.Any(i => i?.ClientRequestId != null) != true)
            return AddBatchAsync(request);

        return OnceMoreIfRacedAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync();

            // Locks the workspace's users until the commit, so its batches go one at a time: the
            // same batch sent twice at once would deadlock on the unique index.
            await _db.WorkspaceUsers.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, u => u.IsActive));

            var result = await AddBatchAsync(request);
            await transaction.CommitAsync();
            return result;
        });
    }

    private async Task<ServiceResult<BatchExpensesResponse>> AddBatchAsync(BatchExpensesRequest request)
    {
        var items = request.Items ?? new List<BatchExpenseItem>();
        if (items.Count is 0 or > BatchExpensesRequest.MaxItems)
            return ServiceResult<BatchExpensesResponse>.Invalid($"Send between 1 and {BatchExpensesRequest.MaxItems} items.");

        var today = await _clock.TodayAsync();
        var date = request.Date ?? today;
        if (EntryDates.Validate(date, today) is { } dateError)
            return ServiceResult<BatchExpensesResponse>.Invalid(dateError);

        var alreadySaved = await AlreadySavedAsync(items.Select(i => i?.ClientRequestId));
        var withReceipt = await WithReceiptAsync(alreadySaved.Values.ToList());
        var categories = await CategoriesAsync();
        var requestIds = new HashSet<Guid>();
        var expenses = new List<Expense>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var expense = new Expense { Date = date, PaymentMethod = PaymentMethod.Cash, ClientRequestId = item?.ClientRequestId };
            var error = item == null
                ? "The item is empty."
                : CheckRequestId(item.ClientRequestId, requestIds);

            if (error == null && item!.ClientRequestId is { } requestId && alreadySaved.TryGetValue(requestId, out var saved))
            {
                expenses.Add(saved);
                continue;
            }

            error ??= Apply(expense, item!.Amount, item.PaymentMethod, item.Description, item.Notes)
                ?? SetCategory(expense, item.CategoryId, categories);

            // Counted from 1, as the user sees the rows.
            if (error != null)
                return ServiceResult<BatchExpensesResponse>.Invalid($"Item {i + 1}: {error}");

            expenses.Add(expense);
            _db.Expenses.Add(expense);
        }

        if (!await SaveAsync())
            return ServiceResult<BatchExpensesResponse>.Invalid(UnknownCategory);

        return ServiceResult<BatchExpensesResponse>.Ok(new BatchExpensesResponse
        {
            Date = date,
            Total = expenses.Sum(e => e.Amount),
            Count = expenses.Count,
            Items = expenses.Select(e => ExpenseMapping.ToResponse(e, withReceipt.Contains(e.Id))).ToList()
        }, expenses.Count == 1 ? "1 expense added." : $"{expenses.Count} expenses added.");
    }

    public async Task<ServiceResult<ExpenseResponse>> UpdateAsync(Guid id, ExpenseRequest request)
    {
        var expense = await _db.Expenses.Include(e => e.Category).FirstOrDefaultAsync(e => e.Id == id);
        if (expense == null)
            return ServiceResult<ExpenseResponse>.NotFound(NotFoundMessage);

        string? error = null;
        // An unchanged date is always fine, even if a time zone change has since made it "tomorrow".
        if (request.Date is { } date && date != expense.Date)
        {
            error = EntryDates.Validate(date, await _clock.TodayAsync());
            expense.Date = date;
        }

        error ??= Apply(expense, request.Amount, request.PaymentMethod, request.Description, request.Notes)
            ?? SetCategory(expense, request.CategoryId, await CategoriesAsync());
        if (error != null)
            return ServiceResult<ExpenseResponse>.Invalid(error);

        return await SaveAsync()
            ? ServiceResult<ExpenseResponse>.Ok(ExpenseMapping.ToResponse(expense, await HasReceiptAsync(id)), "Expense saved.")
            : ServiceResult<ExpenseResponse>.Invalid(UnknownCategory);
    }

    public async Task<ServiceResult<bool>> DeleteAsync(Guid id)
    {
        var expense = await _db.Expenses.FirstOrDefaultAsync(e => e.Id == id);
        if (expense == null)
            return ServiceResult<bool>.NotFound(NotFoundMessage);

        _db.Expenses.Remove(expense);
        await _db.SaveChangesAsync();
        return ServiceResult<bool>.Ok(true, "Expense deleted.");
    }

    // The same request can arrive twice at once. The unique index lets one through; the other runs
    // again and finds what the first one saved.
    private async Task<ServiceResult<T>> OnceMoreIfRacedAsync<T>(Func<Task<ServiceResult<T>>> add)
    {
        try
        {
            return await add();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            _db.ChangeTracker.Clear();
            return await add();
        }
    }

    // The expenses these requests already added, by request ID. Not tracked, so never saved again.
    private async Task<Dictionary<Guid, Expense>> AlreadySavedAsync(IEnumerable<Guid?> requestIds)
    {
        var ids = requestIds.Where(id => id != null).ToList();
        return ids.Count == 0
            ? []
            : await _db.Expenses.AsNoTracking().Include(e => e.Category)
                .Where(e => e.ClientRequestId != null && ids.Contains(e.ClientRequestId))
                .ToDictionaryAsync(e => e.ClientRequestId!.Value);
    }

    private static string? CheckRequestId(Guid? requestId, HashSet<Guid> seen)
    {
        if (requestId == Guid.Empty)
            return EmptyRequestId;
        return requestId != null && !seen.Add(requestId.Value) ? "Another item has the same ClientRequestId." : null;
    }

    private Task<bool> HasReceiptAsync(Guid expenseId) => _db.Receipts.AnyAsync(r => r.ExpenseId == expenseId);

    // Which of these have a receipt, without loading the photos.
    private async Task<HashSet<Guid>> WithReceiptAsync(List<Expense> expenses)
    {
        var ids = expenses.Select(e => e.Id).ToList();
        return (await _db.Receipts.Where(r => ids.Contains(r.ExpenseId)).Select(r => r.ExpenseId).ToListAsync()).ToHashSet();
    }

    // At most 100 per workspace, so all of them are loaded at once.
    private Task<Dictionary<Guid, Category>> CategoriesAsync() => _db.Categories.ToDictionaryAsync(c => c.Id);

    private static string? Apply(Expense expense, decimal? amount, PaymentMethod? paymentMethod, string? description, string? notes)
    {
        if (Money.Validate(amount) is { } amountError)
            return amountError;

        expense.Amount = amount!.Value;
        expense.PaymentMethod = paymentMethod ?? expense.PaymentMethod;
        expense.Description = Validation.Clean(description);
        expense.Notes = Validation.Clean(notes);

        if (expense.Description?.Length > 200)
            return "Description can be up to 200 characters.";
        if (expense.Notes?.Length > 1000)
            return "Notes can be up to 1000 characters.";

        return null;
    }

    private static string? SetCategory(Expense expense, Guid? categoryId, Dictionary<Guid, Category> categories)
    {
        if (categoryId == null || !categories.TryGetValue(categoryId.Value, out var category))
            return categories.Values.All(c => c.IsArchived) ? NoActiveCategories : UnknownCategory;

        // An expense may keep the archived category it already has, but not move to one.
        if (category.IsArchived && category.Id != expense.CategoryId)
            return categories.Values.All(c => c.IsArchived) ? NoActiveCategories : ArchivedCategory;

        expense.CategoryId = category.Id;
        expense.Category = category;
        return null;
    }

    // False when the category was deleted between the check and the save.
    private async Task<bool> SaveAsync()
    {
        try
        {
            await _db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            return false;
        }
    }
}
