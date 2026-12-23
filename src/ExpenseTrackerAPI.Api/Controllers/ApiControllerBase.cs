using ExpenseTrackerAPI.Api.Extensions;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected ActionResult<ApiResponse<T>> Reply<T>(ServiceResult<T> result, int successStatus = StatusCodes.Status200OK)
    {
        if (!result.Success)
            return result.ToErrorResponse();

        var body = new ApiResponse<T> { Success = true, Message = result.Message, Data = result.Data };
        return StatusCode(successStatus, body);
    }

    // The file itself on success; errors keep the usual shape.
    protected IActionResult ReplyFile(ServiceResult<FileContent> result) =>
        result.Success
            ? File(result.Data!.Data, result.Data.ContentType, result.Data.FileName)
            : ServiceResult<object>.From(result).ToErrorResponse();

    // The session of the access token, when one was sent and is valid.
    protected Guid? SessionId =>
        Guid.TryParse(User.FindFirst(TokenClaims.SessionId)?.Value, out var id) ? id : null;
}
