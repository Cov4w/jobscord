using MainServer.Models;

namespace MainServer.Repositories;

public interface IWorkspaceRepository
{
    Task<IReadOnlyList<WorkspaceListItem>> GetMineAsync(Guid userId, CancellationToken ct = default);
    Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct = default);
    Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default);
    Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceMember>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default);
    Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct);
    Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct);
    Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct);
    Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct);
    Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct);
    Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct);
    Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct);
    Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct);
    Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct);
    Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct);
    Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct);
}
