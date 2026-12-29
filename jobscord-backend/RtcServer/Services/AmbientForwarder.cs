using System.Text;
using System.Text.Json;
using RtcServer.Models;

namespace RtcServer.Services;

public interface IAmbientForwarder
{
    Task ForwardChatAsync(WorkspaceMessageDto message);
}

public sealed class AmbientForwarder(
    HttpClient http,
    IConfiguration config,
    ILogger<AmbientForwarder> logger) : IAmbientForwarder
{
    public async Task ForwardChatAsync(WorkspaceMessageDto message)
    {
        var baseUrl = config["AmbientServer:BaseUrl"];
        var secret = config["AmbientServer:InternalSecret"];
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(secret))
            return;

        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                workspace_id = message.WorkspaceId.ToString(),
                uttr_id = $"chat-{message.Id}",
                seq = message.Id,
                speaker_id = message.SenderId.ToString(),
                raw_text = message.Content,
                lang = "ko",
                is_final = true,
                timestamp = DateTime.SpecifyKind(message.CreatedAt, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ"),
                source_type = "chat"
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/internal/events/chat")
            {
                // StringContent sets Content-Length explicitly (JsonContent uses chunked encoding).
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Internal-Secret", secret);
            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                logger.LogWarning("Ambient chat forward returned {StatusCode} for msg {MessageId}", resp.StatusCode, message.Id);
        }
        catch (Exception ex)
        {
            // NFR-13: Ambient/PC2 장애가 실시간 채팅에 영향을 주지 않도록 격리
            logger.LogWarning(ex, "Ambient chat forward failed for msg {MessageId}", message.Id);
        }
    }
}
