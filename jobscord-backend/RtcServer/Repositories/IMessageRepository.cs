using RtcServer.Models;

namespace RtcServer.Repositories;

public interface IMessageRepository
{
    Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(Guid workspaceId, int limit, CancellationToken ct = default);
    Task MarkDirectMessagesAsReadAsync(Guid senderId, Guid receiverId, CancellationToken ct = default);
    Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(Guid userId, Guid otherUserId, int limit, CancellationToken ct = default);
    Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(Guid workspaceId, Guid senderId, string content, CancellationToken ct = default);
    Task<DirectMessageDto> CreateDirectMessageAsync(Guid senderId, Guid receiverId, string content, CancellationToken ct = default);
}
