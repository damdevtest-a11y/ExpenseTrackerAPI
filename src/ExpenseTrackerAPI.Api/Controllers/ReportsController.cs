using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Reports;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/reports")]
public sealed class ReportsController : ApiControllerBase
{
    private readonly IReportService _reports;

    public ReportsController(IReportService reports)
    {
        _reports = reports;
    }

    /// <summary>Total, daily average, change since the previous period, income, and totals by category and payment method. Default: this month so far; up to 366 days.</summary>
    [HttpGet("summary")]
    public async Task<ActionResult<ApiResponse<SummaryResponse>>> Summary(DateOnly? from = null, DateOnly? to = null) =>
        Reply(await _reports.SummaryAsync(from, to));

    /// <summary>One row per day, days with no spending included, for a calendar or streak view. Default: this month so far.</summary>
    [HttpGet("daily-totals")]
    public async Task<ActionResult<ApiResponse<DailyTotalsResponse>>> DailyTotals(DateOnly? from = null, DateOnly? to = null) =>
        Reply(await _reports.DailyTotalsAsync(from, to));

    /// <summary>Income, spending and what's left, month by month. Default: this year.</summary>
    [HttpGet("balance")]
    public async Task<ActionResult<ApiResponse<YearBalanceResponse>>> Balance(int? year = null) =>
        Reply(await _reports.BalanceAsync(year));

    /// <summary>A month's spending against its budgets, and how many days went over each daily limit. Default: this month.</summary>
    [HttpGet("budget-status")]
    public async Task<ActionResult<ApiResponse<MonthBudgetStatusResponse>>> BudgetStatus(string? month = null) =>
        Reply(await _reports.MonthBudgetStatusAsync(month));

    /// <summary>One day's spending against the daily limits. Default: today.</summary>
    [HttpGet("budget-status/daily")]
    public async Task<ActionResult<ApiResponse<DayBudgetStatusResponse>>> DailyBudgetStatus(DateOnly? date = null) =>
        Reply(await _reports.DayBudgetStatusAsync(date));
}
