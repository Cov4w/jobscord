using MainServer.Models;

namespace MainServer.Repositories;

public interface IWorkspaceRepository
{
    Task<IReadOnlyList<WorkspaceDto>> GetMineAsync(Guid userId, CancellationToken ct = default);
    Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct = default);
    Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default);
    Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default);
}
