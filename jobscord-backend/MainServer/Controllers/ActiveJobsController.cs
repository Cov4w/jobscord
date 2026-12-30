using System.Text.Json;
using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController, Authorize, Route("api/workspaces/{workspaceId:guid}/ai/active-jobs")]
public sealed class ActiveJobsController(IWorkspaceMembershipRepository members, IHttpClientFactory clients,
    IConfiguration config, ILogger<ActiveJobsController> logger) : ControllerBase
{
    private sealed record Job(string job_id, Guid workspace_id, string kind, string phase, long seq);

    [HttpGet]
    public async Task<IActionResult> List(Guid workspaceId, CancellationToken ct)
    {
        var viewer = User.GetRequiredUserId();
        if (!await members.IsMemberAsync(workspaceId, viewer, ct)) return Forbid();

        var url = config["AmbientServer:BaseUrl"] ?? config["AMBIENT_SERVER_BASE_URL"];
        var secret = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"];
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(secret)) return Ok(Array.Empty<Job>());

        try
        {
            using var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{url.TrimEnd('/')}/internal/ai/active-jobs?workspace_id={workspaceId}&viewer_id={viewer}");
            request.Headers.Add("X-Internal-Secret", secret);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var jobs = await response.Content.ReadFromJsonAsync<Job[]>(ct);
            if (jobs is null || jobs.Any(j => j is null || j.workspace_id != workspaceId ||
                string.IsNullOrWhiteSpace(j.job_id) || j.kind is not ("minutes" or "approval_card" or "qa") ||
                j.phase != "started" || j.seq < 1))
                throw new JsonException("Invalid active jobs response");
            return Ok(jobs);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to fetch active jobs for workspace {WorkspaceId}", workspaceId);
            return Ok(Array.Empty<Job>());
        }
    }
}
