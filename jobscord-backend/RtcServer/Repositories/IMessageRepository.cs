using RtcServer.Models;

namespace RtcServer.Repositories;

public interface IMessageRepository
{
    Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(Guid workspaceId, int limit, CancellationToken ct = default);
    Task MarkDirectMessagesAsReadAsync(Guid senderId, Guid receiverId, CancellationToken ct = default);
    Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(Guid userId, Guid otherUserId, int limit, CancellationToken ct = default);
    Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(Guid workspaceId, Guid senderId, string content, CancellationToken ct = default);
    // 활성 공통 워크스페이스가 없거나 상대가 탈퇴했으면 저장하지 않고 null (FN-008)
    Task<DirectMessageDto?> CreateDirectMessageAsync(Guid senderId, Guid receiverId, string content, CancellationToken ct = default);
}
