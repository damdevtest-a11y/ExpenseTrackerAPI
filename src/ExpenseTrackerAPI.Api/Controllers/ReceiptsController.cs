using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Receipts;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/expenses/{id:guid}/receipt")]
public sealed class ReceiptsController : ApiControllerBase
{
    // The photo plus the multipart wrapping around it.
    private const long MaxRequestBytes = ReceiptService.MaxUploadBytes + 64 * 1024;

    private readonly IReceiptService _receipts;

    public ReceiptsController(IReceiptService receipts)
    {
        _receipts = receipts;
    }

    /// <summary>Attach a receipt photo (JPEG, PNG or WebP, up to 10 MB), replacing any earlier one. It is stored smaller and without its location data.</summary>
    [HttpPut]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public async Task<ActionResult<ApiResponse<ReceiptResponse>>> Save(Guid id, IFormFile? file)
    {
        await using var stream = file?.OpenReadStream();
        return Reply(await _receipts.SaveAsync(id, stream, file?.Length ?? 0));
    }

    /// <summary>The receipt photo itself, as image/jpeg.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "image/jpeg")]
    public async Task<IActionResult> Get(Guid id) => ReplyFile(await _receipts.GetAsync(id));

    /// <summary>Remove the receipt photo. The expense stays.</summary>
    [HttpDelete]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id) =>
        Reply(await _receipts.DeleteAsync(id));
}
