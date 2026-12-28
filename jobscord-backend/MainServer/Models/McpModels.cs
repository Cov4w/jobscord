using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace MainServer.Models;

public class McpExecuteRequest
{
    [JsonPropertyName("idempotency_key")]
    public required string IdempotencyKey { get; init; }

    [JsonPropertyName("card_id")]
    public required string CardId { get; init; }

    [Range(1, int.MaxValue), JsonPropertyName("expected_version")]
    public required int ExpectedVersion { get; init; }

    [JsonPropertyName("tool_name")]
    public required string ToolName { get; init; }

    [JsonPropertyName("oauth_scope_ref")]
    public required string OAuthScopeRef { get; init; }

    [JsonPropertyName("arguments")]
    public required Dictionary<string, object?> Arguments { get; init; }
}

public sealed class McpPocExecuteRequest : McpExecuteRequest
{
    [JsonPropertyName("assignee_id")]
    public string? AssigneeId { get; init; }
}

public sealed record McpExecuteResponse(
    [property: JsonPropertyName("event_id")] string EventId,
    [property: JsonPropertyName("card_id")] string CardId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("result_id")] string ResultId);
