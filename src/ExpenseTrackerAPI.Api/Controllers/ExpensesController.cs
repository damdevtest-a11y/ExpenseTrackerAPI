using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Service.Export;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/expenses")]
public sealed class ExpensesController : ApiControllerBase
{
    private readonly IExpenseService _expenses;
    private readonly IExportService _export;

    public ExpensesController(IExpenseService expenses, IExportService export)
    {
        _expenses = expenses;
        _export = export;
    }

    /// <summary>Search expenses, a page at a time. With no dates: this month so far. A range can be up to 366 days.</summary>
    /// <param name="filter">Omitted fields don't filter. Search looks in the description and notes.</param>
    /// <param name="sort">date, -date (default), amount, -amount, createdAt or -createdAt.</param>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 100.</param>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<ExpenseResponse>>>> List(
        [FromQuery] ExpenseFilter filter, string? sort = null, int page = 1, int pageSize = 20) =>
        Reply(await _expenses.ListAsync(filter, sort, page, pageSize));

    /// <summary>One day's expenses, newest first, with the total and totals by category. Default: today.</summary>
    [HttpGet("daily")]
    public async Task<ActionResult<ApiResponse<DailyExpensesResponse>>> Daily(DateOnly? date = null) =>
        Reply(await _expenses.GetDayAsync(date));

    /// <summary>What you buy most often (same description, category and amount) in the last 90 days, for one-tap adding.</summary>
    [HttpGet("frequent")]
    public async Task<ActionResult<ApiResponse<List<FrequentExpenseResponse>>>> Frequent(int take = 10) =>
        Reply(await _expenses.FrequentAsync(take));

    /// <summary>Download expenses as a csv or pdf file, with the same filters as the list. Up to 10,000 rows.</summary>
    [HttpGet("export")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "text/csv", "application/pdf")]
    public async Task<IActionResult> Export([FromQuery] ExpenseFilter filter, string? format = null) =>
        ReplyFile(await _export.ExportAsync(filter, format));

    /// <summary>One expense.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<ExpenseResponse>>> Get(Guid id) =>
        Reply(await _expenses.GetAsync(id));

    /// <summary>Add an expense. The date defaults to today and the payment method to Cash.</summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<ExpenseResponse>>> Create(ExpenseRequest request) =>
        Reply(await _expenses.CreateAsync(request), StatusCodes.Status201Created);

    /// <summary>Add 1 to 50 expenses for one day. If any is invalid nothing is saved, and the message names it ("Item 4: ...").</summary>
    [HttpPost("batch")]
    public async Task<ActionResult<ApiResponse<BatchExpensesResponse>>> CreateBatch(BatchExpensesRequest request) =>
        Reply(await _expenses.CreateBatchAsync(request), StatusCodes.Status201Created);

    /// <summary>Replace an expense. An omitted date or payment method is kept; an omitted description or notes is cleared.</summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<ExpenseResponse>>> Update(Guid id, ExpenseRequest request) =>
        Reply(await _expenses.UpdateAsync(id, request));

    /// <summary>Delete an expense.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id) =>
        Reply(await _expenses.DeleteAsync(id));
}
