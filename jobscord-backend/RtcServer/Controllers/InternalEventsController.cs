using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using RtcServer.Hubs;

namespace RtcServer.Controllers;

public record AiCardCreatedEvent(Guid workspace_id, Guid card_id, string action_type, string? title);
public record PmChangedEvent(Guid workspace_id, Guid user_id);
public record AnalysisChangedEvent(string job_id, Guid workspace_id, string kind, string phase, long seq,
    Guid? viewer_id = null);

[ApiController]
[Route("internal/events")]
public sealed class InternalEventsController(
    IHubContext<ChatHub> hub,
    IConfiguration config) : ControllerBase
{
    [HttpPost("ai-cards")]
    public async Task<IActionResult> AiCardCreated(AiCardCreatedEvent ev, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized();
        if (ev.workspace_id == Guid.Empty || ev.card_id == Guid.Empty)
            return BadRequest();

        await hub.Clients.Group(ev.workspace_id.ToString()).SendAsync("ReceiveAiCardCreated", ev, ct);
        return Accepted();
    }

    // FN-003 PM 위임 통지: PmChanged(workspace_id, user_id). user_id는 새 PM이다.
    [HttpPost("pm-changed")]
    public async Task<IActionResult> PmChanged(PmChangedEvent ev, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized();
        if (ev.workspace_id == Guid.Empty || ev.user_id == Guid.Empty)
            return BadRequest();

        await hub.Clients.Group(ev.workspace_id.ToString()).SendAsync("PmChanged", ev.workspace_id, ev.user_id, ct);
        return Accepted();
    }

    [HttpPost("analysis-changed")]
    public async Task<IActionResult> AnalysisChanged(AnalysisChangedEvent ev, CancellationToken ct)
    {
        if (!IsAuthorized()) return Unauthorized();
        if (string.IsNullOrWhiteSpace(ev.job_id) || ev.workspace_id == Guid.Empty ||
            ev.kind is not ("minutes" or "approval_card" or "qa") ||
            ev.phase is not ("started" or "completed" or "failed") || ev.seq < 1)
            return BadRequest();

        IClientProxy target;
        if (ev.kind == "qa")
        {
            if (ev.viewer_id is not Guid viewer || viewer == Guid.Empty) return BadRequest();
            target = hub.Clients.User(viewer.ToString());
        }
        else
            target = hub.Clients.Group(ev.workspace_id.ToString());

        var payload = new { ev.job_id, ev.workspace_id, ev.kind, ev.phase, ev.seq };
        await target.SendAsync("AnalysisChanged", payload, ct);
        return Accepted();
    }

    private bool IsAuthorized()
    {
        var expected = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"];
        var supplied = Request.Headers["X-Internal-Secret"].ToString();
        return !string.IsNullOrWhiteSpace(expected) && !string.IsNullOrEmpty(supplied)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));
    }
}
