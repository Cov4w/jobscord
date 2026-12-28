using MainServer.Models;

namespace MainServer.Services;

public interface IMcpClientService
{
    Task<McpExecuteResponse> ExecuteAsync(McpExecuteRequest request,
        string? oauthAccessToken = null, CancellationToken ct = default);
}
