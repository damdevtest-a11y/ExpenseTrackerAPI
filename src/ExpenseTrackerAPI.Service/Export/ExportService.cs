using System.Globalization;
using System.Text;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Export;

public interface IExportService
{
    Task<ServiceResult<FileContent>> ExportAsync(ExpenseFilter filter, string? format);
}

public sealed class ExportService : IExportService
{
    public const int MaxRows = 10_000;

    private readonly ExpenseDbContext _db;
    private readonly IWorkspaceClock _clock;

    public ExportService(ExpenseDbContext db, IWorkspaceClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<FileContent>> ExportAsync(ExpenseFilter filter, string? format)
    {
        var kind = Validation.Clean(format)?.ToLowerInvariant();
        if (kind is not ("csv" or "pdf"))
            return ServiceResult<FileContent>.Invalid("Format must be csv or pdf.");
        if (DateRange.Resolve(filter.From, filter.To, await _clock.TodayAsync(), out var range) is { } error)
            return ServiceResult<FileContent>.Invalid(error);

        var expenses = await _db.Expenses.AsNoTracking()
            .Include(e => e.Category)
            .Matching(filter, range)
            .OrderBy(e => e.Date).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id)
            .Take(MaxRows + 1)
            .ToListAsync();
        if (expenses.Count > MaxRows)
            return ServiceResult<FileContent>.Invalid($"An export can have up to {MaxRows:N0} expenses. Narrow the date range.");

        var name = $"expenses-{range.From:yyyy-MM-dd}-to-{range.To:yyyy-MM-dd}.{kind}";
        if (kind == "csv")
            return ServiceResult<FileContent>.Ok(new FileContent(Csv(expenses), "text/csv; charset=utf-8", name));

        var workspace = await _db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == _db.CurrentWorkspaceId);
        // Income next to only some of the spending would give a misleading net.
        var income = filter.NarrowsBeyondDates
            ? 0
            : await _db.Income.Where(i => i.Date >= range.From && i.Date <= range.To).SumAsync(i => i.Amount);

        return ServiceResult<FileContent>.Ok(new FileContent(
            ExpensePdf.Render(workspace, range, expenses, income, filter.NarrowsBeyondDates), "application/pdf", name));
    }

    private static byte[] Csv(List<Expense> expenses)
    {
        var csv = new StringBuilder("Date,Description,Category,Payment method,Amount,Notes\r\n");
        foreach (var expense in expenses)
        {
            csv.Append(expense.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                .Append(CsvText(expense.Description)).Append(',')
                .Append(CsvText(expense.Category!.Name)).Append(',')
                .Append(expense.PaymentMethod).Append(',')
                .Append(expense.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(CsvText(expense.Notes)).Append("\r\n");
        }

        // With a byte order mark, or Excel misreads the naira sign and accents.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return encoding.GetPreamble().Concat(encoding.GetBytes(csv.ToString())).ToArray();
    }

    public static string CsvText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        // A spreadsheet runs a cell starting with one of these as a formula; the quote makes it text.
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;

        return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
