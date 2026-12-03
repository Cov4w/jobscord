using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using RtcServer.Models;

namespace RtcServer.Controllers;

[ApiController]
[Route("api/messages")]
[Authorize]
public class MessagesController(IConfiguration config) : ControllerBase
{
    private readonly string _connStr = config.GetConnectionString("DefaultConnection")!;

    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // 1. 워크스페이스 이전 채팅 내역 조회 (최근 50개)
    [HttpGet("workspace/{workspaceId:guid}")]
    public async Task<IActionResult> GetWorkspaceMessages(Guid workspaceId, [FromQuery] int limit = 50)
    {
        await using var conn = new NpgsqlConnection(_connStr);

        // 멤버 권한 확인
        const string checkSql = """
            SELECT EXISTS(
                SELECT 1 FROM workspace_members
                WHERE workspace_id = @WorkspaceId AND user_id = @UserId
            );
            """;
        if (!await conn.ExecuteScalarAsync<bool>(checkSql, new { WorkspaceId = workspaceId, UserId = CurrentUserId }))
            return Forbid();

        const string sql = """
            SELECT id AS Id, workspace_id AS WorkspaceId, sender_id AS SenderId, content AS Content, created_at AS CreatedAt
            FROM workspace_messages
            WHERE workspace_id = @WorkspaceId
            ORDER BY created_at DESC
            LIMIT @Limit;
            """;

        var messages = (await conn.QueryAsync<WorkspaceMessageDto>(sql, new { WorkspaceId = workspaceId, Limit = limit }))
            .Reverse(); // 화면 표시용으로 과거 -> 최신 순 정렬

        return Ok(messages);
    }

    // 2. 1:1 DM 이전 대화 내역 조회 + 자동 읽음 처리
    [HttpGet("dm/{otherUserId:guid}")]
    public async Task<IActionResult> GetDirectMessages(Guid otherUserId, [FromQuery] int limit = 50)
    {
        await using var conn = new NpgsqlConnection(_connStr);

        // 상대가 나에게 보낸 안 읽은 메시지 읽음 처리
        const string readSql = """
            UPDATE direct_messages
            SET is_read = TRUE
            WHERE sender_id = @OtherUserId AND receiver_id = @MyId AND is_read = FALSE;
            """;
        await conn.ExecuteAsync(readSql, new { OtherUserId = otherUserId, MyId = CurrentUserId });

        // 양방향 대화 내역 조회
        const string sql = """
            SELECT id AS Id, sender_id AS SenderId, receiver_id AS ReceiverId, content AS Content, is_read AS IsRead, created_at AS CreatedAt
            FROM direct_messages
            WHERE (sender_id = @MyId AND receiver_id = @OtherUserId)
               OR (sender_id = @OtherUserId AND receiver_id = @MyId)
            ORDER BY created_at DESC
            LIMIT @Limit;
            """;

        var messages = (await conn.QueryAsync<DirectMessageDto>(sql, new
        {
            MyId = CurrentUserId,
            OtherUserId = otherUserId,
            Limit = limit
        })).Reverse();

        return Ok(messages);
    }
}