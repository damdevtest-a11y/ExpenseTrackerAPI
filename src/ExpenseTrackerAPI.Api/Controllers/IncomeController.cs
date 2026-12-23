using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Incomes;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/income")]
public sealed class IncomeController : ApiControllerBase
{
    private readonly IIncomeService _income;

    public IncomeController(IIncomeService income)
    {
        _income = income;
    }

    /// <summary>Income, newest first, a page at a time. Default: this month so far; a range can be up to 366 days.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<IncomeResponse>>>> List(
        DateOnly? from = null, DateOnly? to = null, int page = 1, int pageSize = 20) =>
        Reply(await _income.ListAsync(from, to, page, pageSize));

    /// <summary>One income entry.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<IncomeResponse>>> Get(Guid id) =>
        Reply(await _income.GetAsync(id));

    /// <summary>Add income. The date defaults to today.</summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<IncomeResponse>>> Create(IncomeRequest request) =>
        Reply(await _income.CreateAsync(request), StatusCodes.Status201Created);

    /// <summary>Replace an income entry. An omitted date is kept; omitted notes are cleared.</summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<IncomeResponse>>> Update(Guid id, IncomeRequest request) =>
        Reply(await _income.UpdateAsync(id, request));

    /// <summary>Delete an income entry.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id) =>
        Reply(await _income.DeleteAsync(id));
}
