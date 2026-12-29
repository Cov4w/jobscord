using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainServer.Models;

public record UserDto(Guid Id, string Login, string? Name, string? AvatarUrl);

public record WorkspaceDto(Guid Id, string Name, Guid OwnerId, DateTime CreatedAt, string? RepositoryUrl); // Npgsql은 timestamptz를 DateTime(UTC)으로 읽음

public record CreateWorkspaceRequest(string Name, string? RepositoryUrl = null,
    [property: JsonPropertyName("invite_user_ids")] Guid[]? InviteUserIds = null);

// GET /api/workspaces 항목: 완료한 워크스페이스도 포함하고 내 역할(pm·member)과 상태(active·completed)를 알려준다
public record WorkspaceListItem(Guid Id, string Name, Guid OwnerId, DateTime CreatedAt, string? RepositoryUrl,
    [property: JsonPropertyName("my_role")] string MyRole,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("category")] string? Category);

public record WorkspaceAccess(bool IsPm, bool Completed);

public record WorkspaceMember(Guid Id, string? Name, string? AvatarUrl, bool IsPm);

public record UpdateWorkspaceRepositoryRequest(string? RepositoryUrl);

public record GitHubLinkStatus(bool Connected, string? Username, string? AvatarUrl);

public record MeResponse(UserDto User, string RtcServerUrl, GitHubLinkStatus GitHub);

public record RtcTokenResponse(string Token, DateTime ExpiresAt);

public record ConnectionStatus(string Provider, bool Connected);
public record UserSettings(string Language, string Llm, ConnectionStatus[] Connections);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SettingsPatch
{
    public string? Language { get; init => field = value ?? throw new JsonException(); }
    public string? Llm { get; init => field = value ?? throw new JsonException(); }
}

public record AiConfig(string Provider, string Model, bool Configured);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AiConfigRequest(string Provider, string Model);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record InviteRequest([property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record PmRequest([property: JsonPropertyName("user_ids")] Guid[] UserIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ArchiveRequest(string Category);
public record ArchivedWorkspace(Guid workspace_id, string Name, string Category);
public record Invite(Guid Id, DateTime ExpiresAt);
