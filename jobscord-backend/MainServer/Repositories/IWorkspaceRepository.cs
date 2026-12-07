using MainServer.Models;

namespace MainServer.Repositories;

public interface IWorkspaceRepository
{
    Task<IReadOnlyList<WorkspaceDto>> GetMineAsync(Guid userId, CancellationToken ct = default);
    Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, CancellationToken ct = default);
    Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default);
}
