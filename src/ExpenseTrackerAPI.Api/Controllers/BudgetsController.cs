using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Budgets;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/budgets")]
public sealed class BudgetsController : ApiControllerBase
{
    private readonly IBudgetService _budgets;

    public BudgetsController(IBudgetService budgets)
    {
        _budgets = budgets;
    }

    /// <summary>The budgets of a month (yyyy-MM, default: this month), overall and per category.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<BudgetResponse>>>> List(string? month = null, BudgetPeriod? period = null) =>
        Reply(await _budgets.ListAsync(month, period));

    /// <summary>Set the limit for a month (Monthly) or for each of its days (Daily). Leave categoryId out for the overall limit.</summary>
    [HttpPut]
    public async Task<ActionResult<ApiResponse<BudgetResponse>>> Set(SetBudgetRequest request) =>
        Reply(await _budgets.SetAsync(request));

    /// <summary>Copy a month's budgets into another month. Ones already set there, or for archived categories, are skipped.</summary>
    [HttpPost("copy")]
    public async Task<ActionResult<ApiResponse<CopyBudgetsResponse>>> Copy(CopyBudgetsRequest request) =>
        Reply(await _budgets.CopyAsync(request));

    /// <summary>Remove a budget.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id) =>
        Reply(await _budgets.DeleteAsync(id));
}
