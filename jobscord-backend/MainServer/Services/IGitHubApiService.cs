using MainServer.Models;

namespace MainServer.Services;

public interface IGitHubApiService
{
    Task<GitHubUser> GetUserAsync(string accessToken, CancellationToken ct = default);
    Task<List<GitHubRepo>> GetReposAsync(string accessToken, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetBranchesAsync(string repository, string? accessToken, CancellationToken ct);
    Task<IReadOnlyList<GitHubActivityItem>> GetCommitsAsync(string repository, string? branch, string? accessToken, CancellationToken ct);
    Task<IReadOnlyList<GitHubActivityItem>> GetPullsAsync(string repository, string? branch, string? accessToken, CancellationToken ct);
}
