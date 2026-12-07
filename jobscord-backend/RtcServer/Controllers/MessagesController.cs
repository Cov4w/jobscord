using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RtcServer.Constants;
using RtcServer.Repositories;

namespace RtcServer.Controllers;

[ApiController]
[Route("api/messages")]
[Authorize]
public sealed class MessagesController(
    IMessageRepository messages,
    IWorkspaceMembershipRepository membership) : ControllerBase
{
    // 1. 워크스페이스 이전 채팅 내역 조회 (기본 50개, 최대 100개)
    [HttpGet("workspace/{workspaceId:guid}")]
    public async Task<IActionResult> GetWorkspaceMessages(
        Guid workspaceId,
        [FromQuery] int limit = ChatConstraints.DefaultMessageLimit,
        CancellationToken ct = default)
    {
        var userId = User.GetRequiredUserId();
        if (!await membership.IsMemberAsync(workspaceId, userId, ct))
            return Forbid();

        var clampedLimit = Math.Clamp(limit, ChatConstraints.MinMessageLimit, ChatConstraints.MaxMessageLimit);
        var result = await messages.GetWorkspaceMessagesAsync(workspaceId, clampedLimit, ct);
        return Ok(result);
    }

    // 2. 1:1 DM 이전 대화 내역 조회 + 자동 읽음 처리
    [HttpGet("dm/{otherUserId:guid}")]
    public async Task<IActionResult> GetDirectMessages(
        Guid otherUserId,
        [FromQuery] int limit = ChatConstraints.DefaultMessageLimit,
        CancellationToken ct = default)
    {
        var userId = User.GetRequiredUserId();
        var clampedLimit = Math.Clamp(limit, ChatConstraints.MinMessageLimit, ChatConstraints.MaxMessageLimit);

        // 상대가 나에게 보낸 안 읽은 메시지 읽음 처리
        await messages.MarkDirectMessagesAsReadAsync(otherUserId, userId, ct);

        // 양방향 대화 내역 조회
        var result = await messages.GetDirectMessagesAsync(userId, otherUserId, clampedLimit, ct);
        return Ok(result);
    }
}
