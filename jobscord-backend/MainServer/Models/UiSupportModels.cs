using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainServer.Models;

public record PendingRequest(Guid request_id, Guid invite_id, Guid user_id, string? name, string? avatar_url);

public record ApprovalCard(Guid card_id, Guid workspace_id, string source_type, JsonElement source_ids,
    string action_type, string status, string? assignee_id, JsonElement proposal, string? rationale,
    JsonElement evidence_quotes, int version, [property: JsonPropertyName("idempotency_key")] string IdempotencyKey);

public record CardDetail(ApprovalCard card, JsonElement form, string? execution_status);
public record EditCard(int expected_version, JsonElement? form);
public record RejectCard(int expected_version, string? reason = null);
public record RetryCard(int expected_version, string event_id);
