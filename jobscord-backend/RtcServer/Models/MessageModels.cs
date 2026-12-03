namespace RtcServer.Models;

public record WorkspaceMessageDto(
    long Id,
    Guid WorkspaceId,
    Guid SenderId,
    string Content,
    DateTime CreatedAt // Npgsql은 timestamptz를 DateTime(UTC)으로 읽음 (Dapper record 매핑은 타입이 정확히 같아야 함)
);

public record DirectMessageDto(
    long Id,
    Guid SenderId,
    Guid ReceiverId,
    string Content,
    bool IsRead,
    DateTime CreatedAt // Npgsql은 timestamptz를 DateTime(UTC)으로 읽음 (Dapper record 매핑은 타입이 정확히 같아야 함)
);