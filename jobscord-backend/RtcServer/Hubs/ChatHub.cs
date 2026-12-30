using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RtcServer.Constants;
using RtcServer.Repositories;
using RtcServer.Services;

namespace RtcServer.Hubs;

[Authorize]
public sealed class ChatHub(
    IMessageRepository messages,
    IWorkspaceMembershipRepository membership,
    IAmbientForwarder ambient) : Hub
{
    private Guid CurrentUserId => Context.User.GetRequiredUserId();

    // 1. 워크스페이스 채팅방 입장
    public async Task JoinWorkspace(Guid workspaceId)
    {
        await EnsureWorkspaceMemberAsync(workspaceId);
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
        ValidateContentLength(content);

        await EnsureWorkspaceMemberAsync(workspaceId);

        var savedMsg = await messages.CreateWorkspaceMessageAsync(
            workspaceId,
            CurrentUserId,
            content,
            Context.ConnectionAborted);

        await Clients.Group(workspaceId.ToString()).SendAsync("ReceiveWorkspaceMessage", savedMsg);

        // 비동기 Ambient 전달 (1:1 DM 제외, NFR-13 장애 격리)
        _ = ambient.ForwardChatAsync(savedMsg);
    }

    // 4. 팀원 간 1:1 DM 전송 (FN-008: 활성 공통 워크스페이스가 있는 팀원에게만, 자기 자신은 불가)
    public async Task SendDirectMessage(Guid receiverId, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        ValidateContentLength(content);
        if (receiverId == CurrentUserId) throw new HubException("INVALID_RECIPIENT");

        var savedDm = await messages.CreateDirectMessageAsync(
            CurrentUserId,
            receiverId,
            content,
            Context.ConnectionAborted) ?? throw new HubException("DM_NOT_ALLOWED");

        await Clients.User(receiverId.ToString()).SendAsync("ReceiveDirectMessage", savedDm);
        await Clients.Caller.SendAsync("ReceiveDirectMessage", savedDm);
    }

    private async Task EnsureWorkspaceMemberAsync(Guid workspaceId)
    {
        var isMember = await membership.IsMemberAsync(workspaceId, CurrentUserId, Context.ConnectionAborted);
        if (!isMember)
            throw new HubException("해당 워크스페이스의 멤버가 아닙니다.");
    }

    private static void ValidateContentLength(string content)
    {
        if (content.Length > ChatConstraints.MaxMessageLength)
            throw new HubException($"메시지는 최대 {ChatConstraints.MaxMessageLength}자까지 입력할 수 있습니다.");
    }
}
