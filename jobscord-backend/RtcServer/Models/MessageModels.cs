namespace RtcServer.Models;

public record WorkspaceMessageDto(
    long Id,
    Guid WorkspaceId,
    Guid SenderId,
    string Content,
    DateTimeOffset CreatedAt
);

public record DirectMessageDto(
    long Id,
    Guid SenderId,
    Guid ReceiverId,
    string Content,
    bool IsRead,
    DateTimeOffset CreatedAt
);