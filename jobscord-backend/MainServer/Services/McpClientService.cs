using System.Net;
using System.Text;
using System.Text.Json;
using MainServer.Models;
using MainServer.Options;
using Microsoft.Extensions.Options;

namespace MainServer.Services;

public sealed class McpClientService(HttpClient http, IOptions<McpServerOptions> options) : IMcpClientService
{
    private record ErrorBody(string? Error);

    public async Task<McpExecuteResponse> ExecuteAsync(McpExecuteRequest request,
        string? oauthAccessToken = null, CancellationToken ct = default)
    {
        if (request.ToolName is not ("calendar.create" or "calendar.update" or "calendar.delete"
            or "docs.create" or "issues.create"))
            throw new ArgumentException("TOOL_NOT_ALLOWED", nameof(request.ToolName));

        var url = new Uri(new Uri(options.Value.BaseUrl), "/mcp/execute");
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize<McpExecuteRequest>(request),
                Encoding.UTF8, "application/json")
        };
        message.Headers.Add("X-Internal-Secret", options.Value.InternalSecret);
        if (!string.IsNullOrWhiteSpace(oauthAccessToken))
            message.Headers.Add("X-OAuth-Access-Token", oauthAccessToken);

        using var response = await http.SendAsync(message, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable)
        {
            var code = "UNKNOWN_RESULT";
            try
            {
                var body = await response.Content.ReadFromJsonAsync<ErrorBody>(ct);
                if (body?.Error is "SCOPE_REQUIRED" or "INVALID_ARGUMENTS" or "TOOL_UNAVAILABLE" or "TOOL_NOT_ALLOWED")
                    code = body.Error;
            }
            catch (JsonException) { /* Preserve HTTP status for non-JSON errors. */ }
            throw new HttpRequestException(code, null, response.StatusCode);
        }
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new HttpRequestException("KEY_CONFLICT", null, response.StatusCode);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<McpExecuteResponse>(ct)
            ?? throw new JsonException();
        if (result.EventId != request.IdempotencyKey
            || result.CardId != request.CardId
            || result.Status != "executed"
            || string.IsNullOrWhiteSpace(result.ResultId))
            throw new JsonException("INVALID_MCP_RESPONSE");
        return result;
    }
}
