using System.Net.Http.Json;

namespace MainServer.Services;

public interface IRtcEventPublisher
{
    Task PmChangedAsync(Guid workspaceId, Guid userId);
}

// MainServer → RtcServer 내부 이벤트. 실시간 통지일 뿐이므로 실패해도 원래 요청은 성공으로 두고 기록만 남긴다.
public sealed class RtcEventPublisher(HttpClient http, IConfiguration config, ILogger<RtcEventPublisher> logger) : IRtcEventPublisher
{
    public async Task PmChangedAsync(Guid workspaceId, Guid userId)
    {
        var baseUrl = config["RtcServer:InternalUrl"];
        var secret = config["AmbientServer:InternalSecret"] ?? config["AMBIENT_INTERNAL_SECRET"];
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(secret)) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/internal/events/pm-changed")
            {
                Content = JsonContent.Create(new { workspace_id = workspaceId, user_id = userId })
            };
            req.Headers.Add("X-Internal-Secret", secret);
            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                logger.LogWarning("RtcServer PmChanged push returned {StatusCode} for workspace {WorkspaceId}", resp.StatusCode, workspaceId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "RtcServer PmChanged push failed for workspace {WorkspaceId}", workspaceId);
        }
    }
}
