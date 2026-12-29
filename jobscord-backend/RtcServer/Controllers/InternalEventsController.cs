using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using RtcServer.Hubs;

namespace RtcServer.Controllers;

public record AiCardCreatedEvent(Guid workspace_id, Guid card_id, string action_type, string? title);

[ApiController]
[Route("internal/events")]
public sealed class InternalEventsController(
    IHubContext<ChatHub> hub,
    IConfiguration config) : ControllerBase
{
    [HttpPost("ai-cards")]
    public async Task<IActionResult> AiCardCreated(AiCardCreatedEvent ev, CancellationToken ct)
    {
        var expected = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"];
        var supplied = Request.Headers["X-Internal-Secret"].ToString();
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrEmpty(supplied)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied)))
            return Unauthorized();

        if (ev.workspace_id == Guid.Empty || ev.card_id == Guid.Empty)
            return BadRequest();

        await hub.Clients.Group(ev.workspace_id.ToString()).SendAsync("ReceiveAiCardCreated", ev, ct);
        return Accepted();
    }
}
