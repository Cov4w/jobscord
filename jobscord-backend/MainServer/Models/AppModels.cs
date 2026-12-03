namespace MainServer.Models;

public record UserDto(Guid Id, string Login, string? Name, string? AvatarUrl);

public record WorkspaceDto(Guid Id, string Name, Guid OwnerId, DateTimeOffset CreatedAt);

public record CreateWorkspaceRequest(string Name);

public record MeResponse(UserDto User, string RtcServerUrl);

public record RtcTokenResponse(string Token, DateTime ExpiresAt);
