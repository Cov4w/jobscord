using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainServer.Models;

public record PublicUserDto(Guid Id, string? Name, string? AvatarUrl);

public record PendingRequest(Guid request_id, Guid invite_id, Guid user_id, string? name, string? avatar_url);

public record CardSourceView(string group_id, string label, DateTimeOffset at, string? speaker = null);
public record CardTargetView(string service, string account, bool? connected = null);
public record CardView(string kind, string title, string? summary, JsonElement form, CardSourceView source,
    IReadOnlyList<CardTargetView> targets, IReadOnlyList<object> changes, IReadOnlyList<object> similar_events)
{
    public static CardView From(ApprovalCard card, DateTimeOffset? createdAt = null)
    {
        var form = card.proposal.ValueKind == JsonValueKind.Object ? card.proposal : EmptyObject;
        var kind = card.action_type switch
        {
            "create_event" => "event_create",
            "update_event" => HasTrue(form, "cancel") || ReadString(form, "operation") is "delete" or "cancel" ? "event_cancel" : "event_update",
            "todo" => "todo",
            "decision" => "decision",
            "summary" => card.source_type == "voice" ? "minutes" : "resource",
            "github_issue" => "github_issue",
            _ => card.action_type
        };
        var title = ReadString(form, "title") ?? ReadString(form, "content") ?? kind switch
        {
            "event_create" => "새 일정",
            "event_update" => "일정 변경",
            "event_cancel" => "일정 취소",
            "todo" => "할 일",
            "decision" => "결정",
            "minutes" => "회의록",
            "resource" => "공유 자료",
            "github_issue" => "GitHub 이슈",
            _ => "제안"
        };
        var source = new CardSourceView(
            $"{card.source_type}:{card.workspace_id}",
            card.source_type == "voice" ? "음성 회의" : "팀 채팅",
            createdAt ?? DateTimeOffset.UtcNow);
        IReadOnlyList<CardTargetView> targets = kind switch
        {
            "event_create" or "event_update" or "event_cancel" or "meeting_reservation" =>
                [new("internal", "workspace", true), new("google_calendar", "workspace", null)],
            "github_issue" => [new("github", "personal", null)],
            "todo" when ReadString(form, "target") == "github" || !string.IsNullOrWhiteSpace(ReadScalar(form, "repository_id")) =>
                [new("internal", "workspace", true), new("github", "personal", null)],
            "minutes" or "resource" or "summary" when ReadString(form, "destination") == "google_docs" || ReadString(form, "target") == "google_docs" =>
                [new("internal", "workspace", true), new("google_docs", "personal", null)],
            _ => [new("internal", "workspace", true)]
        };
        return new(kind, title, card.rationale, form, source, targets, [], []);
    }

    private static readonly JsonElement EmptyObject = JsonSerializer.SerializeToElement(new { });

    private static string? ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? ReadScalar(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;

    private static bool HasTrue(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;
}

public record ApprovalCard(Guid card_id, Guid workspace_id, string source_type, JsonElement source_ids,
    string action_type, string status, string? assignee_id, JsonElement proposal, string? rationale,
    JsonElement evidence_quotes, int version, [property: JsonPropertyName("idempotency_key")] string IdempotencyKey,
    string? execution_status = null, CardView? view = null);

public record CardDetail(ApprovalCard card, JsonElement form, string? execution_status);
public record EditCard(int expected_version, JsonElement? form);
public record RejectCard(int expected_version, string? reason = null);
public record RetryCard(int expected_version, string event_id);
