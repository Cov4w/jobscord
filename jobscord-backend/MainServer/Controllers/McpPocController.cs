using System.Net;
using System.Text.Json;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/mcp/poc")]
[Authorize]
public sealed class McpPocController(IMcpClientService client, IUserRepository users) : ControllerBase
{
    [HttpPost("execute")]
    public async Task<IActionResult> Execute(McpPocExecuteRequest request, CancellationToken ct)
    {
        if (request.AssigneeId == "UNASSIGNED")
            return BadRequest(new { error = "UNASSIGNED" });

        var token = request.ToolName == "issues.create"
            ? await users.GetGitHubAccessTokenAsync(User.GetRequiredUserId(), ct)
            : null;
        try
        {
            return Ok(await client.ExecuteAsync(request, token, ct));
        }
        catch (ArgumentException)
        {
            return BadRequest(new { error = "TOOL_NOT_ALLOWED" });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return Conflict(new { error = "KEY_CONFLICT" });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            return BadRequest(new { error = ex.Message is "SCOPE_REQUIRED" or "INVALID_ARGUMENTS"
                or "TOOL_NOT_ALLOWED" ? ex.Message : "INVALID_REQUEST" });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return StatusCode(503, new { error = ex.Message == "TOOL_UNAVAILABLE"
                ? "TOOL_UNAVAILABLE" : "UNKNOWN_RESULT" });
        }
    }
}
