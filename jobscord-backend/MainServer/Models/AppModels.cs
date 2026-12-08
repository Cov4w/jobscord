namespace MainServer.Models;

public record UserDto(Guid Id, string Login, string? Name, string? AvatarUrl);

public record WorkspaceDto(Guid Id, string Name, Guid OwnerId, DateTime CreatedAt, string? RepositoryUrl); // Npgsql은 timestamptz를 DateTime(UTC)으로 읽음

public record CreateWorkspaceRequest(string Name, string? RepositoryUrl = null);

public record UpdateWorkspaceRepositoryRequest(string? RepositoryUrl);

public record GitHubLinkStatus(bool Connected, string? Username, string? AvatarUrl);

public record MeResponse(UserDto User, string RtcServerUrl, GitHubLinkStatus GitHub);

public record RtcTokenResponse(string Token, DateTime ExpiresAt);
