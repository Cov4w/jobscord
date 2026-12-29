using MainServer.Models;

namespace MainServer.Repositories;

public interface IUserRepository
{
    Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken = null, CancellationToken ct = default);
    Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct = default);
    Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct = default);
    Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct = default);
    Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct = default);
    Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct = default);
    Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetVisibleAsync(Guid currentUserId, CancellationToken ct = default) => GetAllAsync(ct);
    Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct);
    Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct);
    Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct);
    Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct);
    Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct);
}
