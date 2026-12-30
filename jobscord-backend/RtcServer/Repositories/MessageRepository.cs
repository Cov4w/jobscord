using Dapper;
using Npgsql;
using RtcServer.Models;

namespace RtcServer.Repositories;

public sealed class MessageRepository(NpgsqlDataSource dataSource) : IMessageRepository
{
    public async Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(
        Guid workspaceId,
        int limit,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT id AS Id, workspace_id AS WorkspaceId, sender_id AS SenderId, content AS Content, created_at AS CreatedAt
            FROM workspace_messages
            WHERE workspace_id = @WorkspaceId
            ORDER BY created_at DESC
            LIMIT @Limit;
            """;

        var cmd = new CommandDefinition(sql, new { WorkspaceId = workspaceId, Limit = limit }, cancellationToken: ct);
        var messages = (await conn.QueryAsync<WorkspaceMessageDto>(cmd)).AsList();
        messages.Reverse(); // 화면 표시용으로 과거 -> 최신 순 정렬
        return messages;
    }

    public async Task MarkDirectMessagesAsReadAsync(
        Guid senderId,
        Guid receiverId,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            UPDATE direct_messages
            SET is_read = TRUE
            WHERE sender_id = @SenderId AND receiver_id = @ReceiverId AND is_read = FALSE;
            """;

        var cmd = new CommandDefinition(sql, new { SenderId = senderId, ReceiverId = receiverId }, cancellationToken: ct);
        await conn.ExecuteAsync(cmd);
    }

    public async Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(
        Guid userId,
        Guid otherUserId,
        int limit,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            SELECT id AS Id, sender_id AS SenderId, receiver_id AS ReceiverId, content AS Content, is_read AS IsRead, created_at AS CreatedAt
            FROM direct_messages
            WHERE (sender_id = @MyId AND receiver_id = @OtherUserId)
               OR (sender_id = @OtherUserId AND receiver_id = @MyId)
            ORDER BY created_at DESC
            LIMIT @Limit;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { MyId = userId, OtherUserId = otherUserId, Limit = limit },
            cancellationToken: ct);

        var messages = (await conn.QueryAsync<DirectMessageDto>(cmd)).AsList();
        messages.Reverse();
        return messages;
    }

    public async Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(
        Guid workspaceId,
        Guid senderId,
        string content,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            INSERT INTO workspace_messages (workspace_id, sender_id, content)
            VALUES (@WorkspaceId, @SenderId, @Content)
            RETURNING id AS Id, workspace_id AS WorkspaceId, sender_id AS SenderId, content AS Content, created_at AS CreatedAt;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { WorkspaceId = workspaceId, SenderId = senderId, Content = content },
            cancellationToken: ct);

        return await conn.QuerySingleAsync<WorkspaceMessageDto>(cmd);
    }

    public async Task<DirectMessageDto?> CreateDirectMessageAsync(
        Guid senderId,
        Guid receiverId,
        string content,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        const string sql = """
            INSERT INTO direct_messages (sender_id, receiver_id, content)
            SELECT @SenderId, @ReceiverId, @Content
            WHERE EXISTS (
                SELECT 1
                FROM workspace_members s
                JOIN workspace_members r ON r.workspace_id = s.workspace_id
                JOIN workspaces w ON w.id = s.workspace_id
                JOIN users u ON u.id = r.user_id
                WHERE s.user_id = @SenderId AND r.user_id = @ReceiverId
                  AND w.archived_at IS NULL AND u.deleted_at IS NULL
            )
            RETURNING id AS Id, sender_id AS SenderId, receiver_id AS ReceiverId, content AS Content, is_read AS IsRead, created_at AS CreatedAt;
            """;

        var cmd = new CommandDefinition(
            sql,
            new { SenderId = senderId, ReceiverId = receiverId, Content = content },
            cancellationToken: ct);

        return await conn.QuerySingleOrDefaultAsync<DirectMessageDto>(cmd);
    }
}
