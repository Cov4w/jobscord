namespace MainServer.Options;

public sealed class McpServerOptions
{
    public const string SectionName = "McpServer";
    public string BaseUrl { get; init; } = "http://localhost:8090";
    public string InternalSecret { get; init; } = "dev-mcp-secret-change-me";
    public string ExecutionMode { get; init; } = "mock";
}
