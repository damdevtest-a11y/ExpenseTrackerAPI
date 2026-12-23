using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Account;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/me")]
public sealed class MeController : ApiControllerBase
{
    private readonly IAccountService _account;

    public MeController(IAccountService account)
    {
        _account = account;
    }

    /// <summary>The signed-in user and their workspace (name, currency, time zone).</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<MeResponse>>> Get() =>
        Reply(await _account.GetMeAsync());

    /// <summary>Change your name or the workspace's name, currency or time zone. Omitted fields are kept.</summary>
    [HttpPut]
    public async Task<ActionResult<ApiResponse<MeResponse>>> Update(UpdateMeRequest request) =>
        Reply(await _account.UpdateMeAsync(request));

    /// <summary>Delete the account: every session ends and it can't be opened again. The data is kept in the database. Needs the password.</summary>
    [HttpDelete]
    public async Task<ActionResult<ApiResponse<bool>>> Delete([FromBody] DeleteAccountRequest request) =>
        Reply(await _account.DeleteMeAsync(request));
}
