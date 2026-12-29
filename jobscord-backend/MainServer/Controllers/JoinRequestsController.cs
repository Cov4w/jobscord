using Jobscord.Shared.Security;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController, Authorize, Route("api/workspaces/{workspaceId:guid}")]
public sealed class JoinRequestsController(IWorkspaceRepository workspaces, IJoinRequestRepository requests) : ControllerBase
{
    [HttpGet("join-requests")]
    public Task<IActionResult> List(Guid workspaceId, CancellationToken ct) => Pending(workspaceId, false, ct);

    [HttpGet("reissue-requests")]
    public Task<IActionResult> Reissues(Guid workspaceId, CancellationToken ct) => Pending(workspaceId, true, ct);

    private async Task<IActionResult> Pending(Guid workspaceId, bool reissue, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, User.GetRequiredUserId(), ct)) return Forbid();
        return Ok(await requests.ListAsync(workspaceId, reissue, ct));
    }

    [HttpPost("join-requests/{requestId:guid}/reject"), Mutation]
    public async Task<IActionResult> Reject(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, User.GetRequiredUserId(), ct) is { } denied) return denied;
        return await requests.RejectAsync(workspaceId, requestId, ct)
            ? NoContent() : Conflict(new { error = "REQUEST_NOT_PENDING" });
    }
}
