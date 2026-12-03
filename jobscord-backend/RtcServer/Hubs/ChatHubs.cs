using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RtcServer.Models;

namespace RtcServer.Hubs;

[Authorize]
public class ChatHub(IConfiguration config) : Hub
{
    private readonly string _connStr = config.GetConnectionString("DefaultConnection")!;

    private Guid CurrentUserId =>
        Guid.Parse(Context.User!.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // 1. 워크스페이스 채팅방 입장
    public async Task JoinWorkspace(Guid workspaceId)
    {
        await using var conn = new NpgsqlConnection(_connStr);

        const string checkSql = """
            SELECT EXISTS(
                SELECT 1 FROM workspace_members
                WHERE workspace_id = @WorkspaceId AND user_id = @UserId
            );
            """;

        var isMember = await conn.ExecuteScalarAsync<bool>(checkSql, new
        {
            WorkspaceId = workspaceId,
            UserId = CurrentUserId
        });

        if (!isMember)
            throw new HubException("해당 워크스페이스의 멤버가 아닙니다.");

        await Groups.AddToGroupAsync(Context.ConnectionId, workspaceId.ToString());
    }

    // 2. 워크스페이스 채팅방 퇴장
    public async Task LeaveWorkspace(Guid workspaceId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, workspaceId.ToString());
    }

    // 3. 워크스페이스 단체 메시지 전송
    public async Task SendWorkspaceMessage(Guid workspaceId, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        await using var conn = new NpgsqlConnection(_connStr);

        const string insertSql = """
            INSERT INTO workspace_messages (workspace_id, sender_id, content)
            VALUES (@WorkspaceId, @SenderId, @Content)
            RETURNING id AS Id, workspace_id AS WorkspaceId, sender_id AS SenderId, content AS Content, created_at AS CreatedAt;
            """;

        var savedMsg = await conn.QuerySingleAsync<WorkspaceMessageDto>(insertSql, new
        {
            WorkspaceId = workspaceId,
            SenderId = CurrentUserId,
            Content = content
        });

        await Clients.Group(workspaceId.ToString()).SendAsync("ReceiveWorkspaceMessage", savedMsg);
    }

    // 4. 유저 간 1:1 DM 전송
    public async Task SendDirectMessage(Guid receiverId, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        await using var conn = new NpgsqlConnection(_connStr);

        const string insertSql = """
            INSERT INTO direct_messages (sender_id, receiver_id, content)
            VALUES (@SenderId, @ReceiverId, @Content)
            RETURNING id AS Id, sender_id AS SenderId, receiver_id AS ReceiverId, content AS Content, is_read AS IsRead, created_at AS CreatedAt;
            """;

        var savedDm = await conn.QuerySingleAsync<DirectMessageDto>(insertSql, new
        {
            SenderId = CurrentUserId,
            ReceiverId = receiverId,
            Content = content
        });

        await Clients.User(receiverId.ToString()).SendAsync("ReceiveDirectMessage", savedDm);

        if (receiverId != CurrentUserId)
        {
            await Clients.Caller.SendAsync("ReceiveDirectMessage", savedDm);
        }
    }
}