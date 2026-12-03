namespace MainServer.Models;

public record UserDto(Guid Id, string Login, string? Name, string? AvatarUrl);

public record WorkspaceDto(Guid Id, string Name, Guid OwnerId, DateTime CreatedAt); // Npgsql은 timestamptz를 DateTime(UTC)으로 읽음

public record CreateWorkspaceRequest(string Name);

public record MeResponse(UserDto User, string RtcServerUrl);

public record RtcTokenResponse(string Token, DateTime ExpiresAt);
