using MainServer.Models;

namespace MainServer.Repositories;

public interface IUserRepository
{
    Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, CancellationToken ct = default);
    Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default);
}
